using System.Globalization;
using Twinput.Contracts;

namespace Twinput.Phone.Dongle;

/// <summary>
/// The dongle's serial line protocol (docs/dongle.md, version 1): formatting commands and parsing replies.
/// Pure functions so they can be tested without a dongle.
/// </summary>
public static class DongleProtocol
{
    public const int Version = 1;
    public const string StatusCommand = "S";
    public const string ReleaseCommand = "R";

    /// <summary>The largest relative move one mouse report carries (the firmware's report uses int16, −32767…32767).</summary>
    public const int MaxMove = 32767;

    /// <summary>One <c>M</c> line. The wheel is clamped to −127…127 and the buttons to the five defined bits.</summary>
    public static string Mouse(int dx, int dy, PhoneMouseButtons buttons, int wheel)
        => string.Create(CultureInfo.InvariantCulture,
            $"M {Math.Clamp(dx, -MaxMove, MaxMove)} {Math.Clamp(dy, -MaxMove, MaxMove)} {(int)buttons & 0x1F} {Math.Clamp(wheel, -127, 127)}");

    /// <summary>A move of any size split into <c>M</c> lines that each fit one report (the wheel goes with the first).</summary>
    public static IEnumerable<string> MouseChunked(long dx, long dy, PhoneMouseButtons buttons, int wheel)
    {
        do
        {
            int sx = (int)Math.Clamp(dx, -MaxMove, MaxMove), sy = (int)Math.Clamp(dy, -MaxMove, MaxMove);
            yield return Mouse(sx, sy, buttons, wheel);
            dx -= sx;
            dy -= sy;
            wheel = 0;
        } while (dx != 0 || dy != 0);
    }

    /// <summary>One <c>K</c> line: modifiers and up to six HID usages in hex. Trailing zero keys are left out.</summary>
    public static string Keyboard(byte modifiers, ReadOnlySpan<byte> keys)
    {
        int n = Math.Min(keys.Length, 6);
        while (n > 0 && keys[n - 1] == 0) n--;
        var parts = new string[n + 2];
        parts[0] = "K";
        parts[1] = modifiers.ToString("X", CultureInfo.InvariantCulture);
        for (int i = 0; i < n; i++) parts[i + 2] = keys[i].ToString("X", CultureInfo.InvariantCulture);
        return string.Join(' ', parts);
    }

    /// <summary>
    /// Parses <c>STATUS proto=1 fw=0.1.0 ble=connected bonds=1 …</c>. Unknown fields are ignored. Null when the line is not a status line.
    /// </summary>
    public static DongleStatus? ParseStatus(string line)
    {
        if (!line.StartsWith("STATUS ", StringComparison.Ordinal)) return null;
        var f = ParseFields(line.AsSpan(7));
        if (!f.TryGetValue("proto", out var p) || !int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out int proto)) return null;
        return new DongleStatus(
            proto,
            f.GetValueOrDefault("fw") ?? "",
            ParseBle(f.GetValueOrDefault("ble")),
            int.TryParse(f.GetValueOrDefault("bonds"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int b) ? Math.Max(b, 0) : 0,
            f.GetValueOrDefault("name"),
            f.GetValueOrDefault("pairing") switch { "open" => true, "closed" => false, _ => null },
            int.TryParse(f.GetValueOrDefault("left"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int left) ? left : 0,
            ParseScreenFields(f),
            f.GetValueOrDefault("chip"));
    }

    /// <summary>
    /// Parses <c>EVENT pairing=&lt;kind&gt; …</c> (firmware 0.2.0+): open (seconds=), closed, passkey (passkey=), paired,
    /// failed (reason=), rejected. Null for any other line.
    /// </summary>
    public static DonglePairingEvent? ParsePairingEvent(string line)
    {
        if (!line.StartsWith("EVENT ", StringComparison.Ordinal)) return null;
        var f = ParseFields(line.AsSpan(6));
        if (!f.TryGetValue("pairing", out var kind)) return null;
        return new DonglePairingEvent(
            kind,
            int.TryParse(f.GetValueOrDefault("seconds"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int s) ? s : null,
            f.GetValueOrDefault("passkey"),
            f.GetValueOrDefault("reason"));
    }

    /// <summary>
    /// Parses <c>EVENT screen w=… h=… rot=… fold=…</c> (firmware 0.4.0+): the phone app's report of the pointer screen.
    /// Null for any other line or an invalid report.
    /// </summary>
    public static PhoneScreenReport? ParseScreenEvent(string line)
    {
        if (!line.StartsWith("EVENT screen ", StringComparison.Ordinal)) return null;
        var f = ParseFields(line.AsSpan(6));
        return Int(f, "w") is int w and > 0 && Int(f, "h") is int h and > 0 && Int(f, "rot") is int r and >= 0 and <= 3
            ? new PhoneScreenReport(w, h, r, (PhoneFold)Math.Clamp(Int(f, "fold") ?? 0, 0, 3))
            : null;
    }

    /// <summary>Parses <c>EVENT model name=…</c>. Null for any other line.</summary>
    public static string? ParseModelEvent(string line)
    {
        if (!line.StartsWith("EVENT model ", StringComparison.Ordinal)) return null;
        var name = ParseFields(line.AsSpan(6)).GetValueOrDefault("name");
        return name is null or "-" ? null : name;
    }

    /// <summary>STATUS fields <c>screen=WxH rot= fold=</c>, or <c>screen=none</c>.</summary>
    private static PhoneScreenReport? ParseScreenFields(Dictionary<string, string> f)
    {
        var s = f.GetValueOrDefault("screen");
        if (s == null || s == "none") return null;
        int x = s.IndexOf('x');
        if (x <= 0) return null;
        if (!int.TryParse(s[..x], NumberStyles.Integer, CultureInfo.InvariantCulture, out int w) ||
            !int.TryParse(s[(x + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int h) || w <= 0 || h <= 0) return null;
        return new PhoneScreenReport(w, h, Math.Clamp(Int(f, "rot") ?? 0, 0, 3), (PhoneFold)Math.Clamp(Int(f, "fold") ?? 0, 0, 3));
    }

    private static int? Int(Dictionary<string, string> f, string key)
        => int.TryParse(f.GetValueOrDefault(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : null;

    /// <summary><c>P &lt;seconds&gt;</c>: open pairing for 1–600 s, or close it with 0.</summary>
    public static string Pairing(int seconds) => string.Create(CultureInfo.InvariantCulture, $"P {Math.Clamp(seconds, 0, 600)}");

    public const string ForgetBondsCommand = "B";

    /// <summary><c>N &lt;6 digits&gt;</c>: the passkey the phone shows, for keyboard-entry pairing (firmware 0.2.1+).</summary>
    public static string PasskeyAnswer(string passkey) => "N " + passkey;

    /// <summary>First firmware with media keys (<c>C</c>) and a settable name (<c>L</c>, <c>name=Twinput-…</c>).</summary>
    public static readonly System.Version MediaAndNameFirmware = new(0, 5, 0);

    /// <summary>True when the STATUS <c>fw=</c> value is <see cref="MediaAndNameFirmware"/> or later.</summary>
    public static bool SupportsMediaAndName(string? firmware)
        => System.Version.TryParse(firmware, out var v) && v >= MediaAndNameFirmware;

    /// <summary><c>C &lt;usage hex&gt; &lt;1|0&gt;</c>: one media key (Consumer page usage) pressed or released (firmware 0.5.0+).</summary>
    public static string ConsumerKey(ushort usage, bool down)
        => string.Create(CultureInfo.InvariantCulture, $"C {usage:X} {(down ? 1 : 0)}");

    /// <summary><c>L &lt;suffix&gt;</c>: stores the name suffix; <c>L</c> alone returns to the default name (firmware 0.5.0+).</summary>
    public static string SetName(string suffix) => suffix.Length == 0 ? "L" : "L " + suffix;

    /// <summary>Parses <c>EVENT name=&lt;full name&gt;</c>, the dongle's answer to <c>L</c>. Null for any other line.</summary>
    public static string? ParseNameEvent(string line)
    {
        if (!line.StartsWith("EVENT name=", StringComparison.Ordinal)) return null;
        var name = ParseFields(line.AsSpan(6)).GetValueOrDefault("name");
        return string.IsNullOrEmpty(name) ? null : name;
    }

    /// <summary>Parses <c>EVENT ble=&lt;state&gt;</c>. Null for any other line (other events are diagnostics only).</summary>
    public static DongleBle? ParseBleEvent(string line)
    {
        if (!line.StartsWith("EVENT ", StringComparison.Ordinal)) return null;
        var f = ParseFields(line.AsSpan(6));
        return f.TryGetValue("ble", out var v) ? ParseBle(v) : null;
    }

    public static DongleBle ParseBle(string? value) => value switch
    {
        "connected" => DongleBle.Connected,
        "advertising" => DongleBle.Advertising,
        _ => DongleBle.Off,
    };

    private static Dictionary<string, string> ParseFields(ReadOnlySpan<char> s)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in s.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            if (eq > 0) d[part[..eq]] = part[(eq + 1)..];
        }
        return d;
    }
}

public enum DongleBle { Off, Advertising, Connected }

/// <summary>
/// A parsed STATUS reply. <paramref name="PairingOpen"/> is null for firmware without pairing control (before 0.2.0).
/// <paramref name="Chip"/> is the <c>chip=</c> value of firmware 0.6.0+ (<c>esp32s3</c>, <c>esp32c3</c>), null before.
/// </summary>
public sealed record DongleStatus(int Proto, string Firmware, DongleBle Ble, int Bonds,
    string? Name = null, bool? PairingOpen = null, int PairingSecondsLeft = 0, PhoneScreenReport? Screen = null, string? Chip = null);

public enum PhoneFold { Unknown = 0, Folded = 1, HalfOpen = 2, Open = 3 }

/// <summary>
/// The phone app's report of the display the pointer is on (companion service, firmware 0.4.0+): size in pixels in the
/// current orientation, rotation in quarter turns, fold state.
/// </summary>
public sealed record PhoneScreenReport(int Width, int Height, int Rotation, PhoneFold Fold);

/// <summary>A parsed <c>EVENT pairing=…</c> line.</summary>
public sealed record DonglePairingEvent(string Kind, int? Seconds, string? Passkey, string? Reason);
