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

    /// <summary>
    /// `dumpsys activity activities` → the top resumed activity of each display: display id → (package, task id).
    /// </summary>
    public static Dictionary<int, (string Package, int TaskId)> ParseTopActivities(string dumpsysActivities)
    {
        var result = new Dictionary<int, (string, int)>();
        int display = -1;
        foreach (var line in dumpsysActivities.Split('\n'))
        {
            var d = Regex.Match(line, @"^\s*Display #(\d+)");
            if (d.Success) { display = int.Parse(d.Groups[1].Value, CultureInfo.InvariantCulture); continue; }
            var t = Regex.Match(line, @"topResumedActivity=ActivityRecord\{\S+ u\d+ ([A-Za-z0-9_.]+)/\S* t(\d+)");
            if (t.Success && display >= 0 && !result.ContainsKey(display))
                result[display] = (t.Groups[1].Value, int.Parse(t.Groups[2].Value, CultureInfo.InvariantCulture));
        }
        return result;
    }

    /// <summary>`cmd wifi status` → (enabled, connected network name or null).</summary>
    public static (bool? Enabled, string? Network) ParseWifi(string text)
    {
        bool? enabled = text.Contains("Wifi is enabled", StringComparison.Ordinal) ? true
            : text.Contains("Wifi is disabled", StringComparison.Ordinal) ? false : null;
        var m = Regex.Match(text, @"(?:connected to|SSID:) ""([^""]+)""");
        string? name = m.Success && !m.Groups[1].Value.Contains("unknown ssid", StringComparison.OrdinalIgnoreCase) ? m.Groups[1].Value : null;
        return (enabled, name);
    }

    /// <summary>"AudioManager.getStreamVolume(3) -> 6" and "getStreamMaxVolume(3) -> 15" → (6, 15).</summary>
    public static (int Level, int Max)? ParseVolume(string text, int stream)
    {
        var v = Regex.Match(text, $@"getStreamVolume\({stream}\) -> (\d+)");
        var max = Regex.Match(text, $@"getStreamMaxVolume\({stream}\) -> (\d+)");
        return v.Success && max.Success
            ? (int.Parse(v.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(max.Groups[1].Value, CultureInfo.InvariantCulture))
            : null;
    }

    /// <summary>"KEY=value" lines printed by the status command (e.g. "BT=1").</summary>
    public static string? ParseTagged(string text, string key)
    {
        var m = Regex.Match(text, $@"(?m)^{Regex.Escape(key)}=(.*?)\s*$");
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>`dumpsys window` → whether the lock screen (keyguard) is showing (isKeyguardShowing=true|false).</summary>
    public static bool? ParseKeyguardShowing(string dumpsysWindow)
    {
        var m = Regex.Match(dumpsysWindow, @"isKeyguardShowing=(true|false)");
        return m.Success ? m.Groups[1].Value == "true" : null;
    }

    /// <summary>`dumpsys window` → the display that currently has input focus (mTopFocusedDisplayId).</summary>
    public static int? ParseTopFocusedDisplay(string dumpsysWindow)
    {
        var m = Regex.Match(dumpsysWindow, @"mTopFocusedDisplayId=(-?\d+)");
        return m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    /// <summary>"com.kakao.talk"-style input (dots, no spaces) is taken as a package name, so no app list is needed.</summary>
    public static bool LooksLikePackage(string s)
        => Regex.IsMatch(s.Trim(), @"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z0-9_]+)+$");

    /// <summary>`cmd package resolve-activity --brief …` → "package/.Activity" (the last line with a slash), or null.</summary>
    public static string? ParseResolvedActivity(string output)
        => output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => Regex.IsMatch(l, @"^[A-Za-z0-9_.]+/[A-Za-z0-9_.$]+$"));

    /// <summary>scrcpy-server log line "New display: 1080x2160/420 (id=6)" → 6.</summary>
    public static int? ParseNewDisplayId(string line)
    {
        var m = Regex.Match(line, @"New display: \d+x\d+/\d+ \(id=(\d+)\)");
        return m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    /// <summary>`dumpsys SurfaceFlinger --display-id` → ids of virtual displays named "scrcpy" (for `screencap -d`).</summary>
    public static List<string> ParseScrcpyVirtualDisplays(string output)
        => Regex.Matches(output, @"Display (\d+) \(Virtual display\): displayName=""scrcpy""").Select(m => m.Groups[1].Value).ToList();

    /// <summary>`dumpsys input` → logical size of the active screen behind display 0 (used to size the AI display).</summary>
    public static (int W, int H)? ParseMainSize(string dumpsysInput)
    {
        foreach (Match m in Regex.Matches(dumpsysInput, @"Viewport INTERNAL: displayId=0,.*?logicalFrame=\[0, 0, (\d+), (\d+)\].*?isActive=\[?(1|true)"))
            return (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
        return null;
    }

    /// <summary>
    /// Size of the AI's virtual display: phone-like portrait (at most 1080x2160) and never larger than the main screen,
    /// because uiautomator clips element bounds to the main screen's size (measured: elements below the main screen's
    /// height came back as [0,0][0,0]). Even numbers, as encoders prefer.
    /// </summary>
    public static (int W, int H) VirtualDisplaySize(int mainW, int mainH, int maxW = 1080, int maxH = 2160)
        => (Math.Min(maxW, mainW) & ~1, Math.Min(maxH, mainH) & ~1);

    [GeneratedRegex(@"Viewport INTERNAL: displayId=(\d+), uniqueId='?local:(\d+)'?.*?isActive=\[?(?:(1)|0|true|false)")]
    private static partial Regex ViewportRegex();

    [GeneratedRegex(@"mCurrentFocus=Window\{\S+ u\d+ ([A-Za-z0-9_.]+)(?:/|\})")]
    private static partial Regex CurrentFocusRegex();

    [GeneratedRegex(@"mFocusedApp=ActivityRecord\{\S+ u\d+ ([A-Za-z0-9_.]+)/")]
    private static partial Regex FocusedAppRegex();

    [GeneratedRegex(@"^\s([*-])\s(.+?)\s+([A-Za-z][A-Za-z0-9_]*(?:\.[A-Za-z0-9_]+)+)\s*$")]
    private static partial Regex AppLineRegex();

    /// <summary>Where the mouse cursor is, from <see cref="PhoneSession.PointerCommand"/> output.</summary>
    public readonly record struct PointerInfo(double X, double Y, int Width, int Height);

    /// <summary>
    /// The cursor position of the input device named <paramref name="deviceName"/> in screen coordinates, or null when
    /// it has no hover position yet. The hover position is in the display's natural (unrotated) orientation, so it is
    /// turned with the cursor viewport's orientation. Fold7 inner screen, orientation 1, 2184x1968: a cursor pushed to
    /// the top-left corner reads (1968, 0).
    /// </summary>
    public static PointerInfo? ParsePointer(string text, string deviceName)
    {
        var dev = Regex.Match(text, @"Device (\d+): " + Regex.Escape(deviceName) + @"\s*$", RegexOptions.Multiline);
        var vp = CursorViewportRegex().Match(text);
        if (!dev.Success || !vp.Success) return null;
        // While a button is held the mouse is listed under touchingPointers (its hover entry may be stale then).
        string prefix = @"DeviceId\(" + dev.Groups[1].Value + @"\):\[[^\n]*?";
        const string at = @"Pointers=\[Pointer\(id=\d+, MOUSE\) at \((-?[\d.]+), (-?[\d.]+)\)";
        var hover = Regex.Match(text, prefix + "touching" + at);
        if (!hover.Success) hover = Regex.Match(text, prefix + "hovering" + at);
        if (!hover.Success) return null;
        int orientation = int.Parse(vp.Groups[1].Value, CultureInfo.InvariantCulture);
        int w = int.Parse(vp.Groups[4].Value, CultureInfo.InvariantCulture) - int.Parse(vp.Groups[2].Value, CultureInfo.InvariantCulture);
        int h = int.Parse(vp.Groups[5].Value, CultureInfo.InvariantCulture) - int.Parse(vp.Groups[3].Value, CultureInfo.InvariantCulture);
        double x = double.Parse(hover.Groups[1].Value, CultureInfo.InvariantCulture);
        double y = double.Parse(hover.Groups[2].Value, CultureInfo.InvariantCulture);
        var (sx, sy) = orientation switch
        {
            1 => (y, h - x),
            2 => (w - x, h - y),
            3 => (w - y, x),
            _ => (x, y),
        };
        return new PointerInfo(sx, sy, w, h);
    }

    [GeneratedRegex(@"MouseCursorController:\s*\n\s*viewport: Viewport \w+: displayId=0,.*?orientation=(\d).*?logicalFrame=\[(-?\d+), (-?\d+), (-?\d+), (-?\d+)\]")]
    private static partial Regex CursorViewportRegex();

    /// <summary>
    /// `dumpsys lock_settings` "CredentialType: PIN" → "PIN", "pattern", "password"; null for none or unknown.
    /// </summary>
    /// <summary>
    /// `dumpsys trust` "deviceLocked=1": a credential is needed to get past the lock screen (0: a swipe is enough,
    /// either no PIN is set or a trust agent such as Smart Lock keeps the phone unlocked). Null when not printed.
    /// </summary>
    public static bool? ParseDeviceLocked(string text)
    {
        var m = Regex.Match(text, @"deviceLocked=(\d)");
        return m.Success ? m.Groups[1].Value != "0" : null;
    }

    public static string? ParseCredentialType(string text)
    {
        var m = Regex.Match(text, @"CredentialType:\s*(\w+)");
        if (!m.Success) return null;
        string v = m.Groups[1].Value.ToUpperInvariant();
        return v.Contains("PIN") ? "PIN" : v.Contains("PATTERN") ? "pattern" : v.Contains("PASSWORD") ? "password" : null;
    }
}
