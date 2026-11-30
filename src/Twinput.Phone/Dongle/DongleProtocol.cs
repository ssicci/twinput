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
            int.TryParse(f.GetValueOrDefault("bonds"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int b) ? b : 0);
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

/// <summary>A parsed STATUS reply.</summary>
public sealed record DongleStatus(int Proto, string Firmware, DongleBle Ble, int Bonds);
