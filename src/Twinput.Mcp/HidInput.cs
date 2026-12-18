using System.Text;

namespace Twinput.Mcp;

/// <summary>
/// Real mouse and keyboard input for apps that ignore touch and paste, such as remote-desktop clients (Parsec
/// forwards only events from an input device it can see: a shell-injected mouse wheel did nothing, measured
/// 2026-12-18). The scrcpy server creates a UHID mouse and keyboard; the phone treats them as hardware, the same path
/// the tray app uses. Pure encoding and mapping only (unit-tested); sending lives in <see cref="ScrcpyChannel"/>.
/// HID integers are little-endian; no report ids (each device is its own UHID device).
/// </summary>
internal static class HidInput
{
    /// <summary>UHID ids of this server's devices (per scrcpy connection, so the tray app's ids do not collide).</summary>
    public const ushort KeyboardId = 1;
    public const ushort MouseId = 2;

    /// <summary>
    /// Relative mouse: 5 buttons + 3 padding bits, X/Y 16 bit, vertical wheel 8 bit, horizontal wheel (AC Pan) 8 bit.
    /// Report = [buttons][xLo][xHi][yLo][yHi][wheel][pan] (7 bytes).
    /// </summary>
    public static ReadOnlySpan<byte> MouseDescriptor =>
    [
        0x05, 0x01,       // Usage Page (Generic Desktop)
        0x09, 0x02,       // Usage (Mouse)
        0xA1, 0x01,       // Collection (Application)
        0x09, 0x01,       //   Usage (Pointer)
        0xA1, 0x00,       //   Collection (Physical)
        0x05, 0x09,       //     Usage Page (Button)
        0x19, 0x01,       //     Usage Minimum (1)
        0x29, 0x05,       //     Usage Maximum (5)
        0x15, 0x00,       //     Logical Minimum (0)
        0x25, 0x01,       //     Logical Maximum (1)
        0x95, 0x05,       //     Report Count (5)
        0x75, 0x01,       //     Report Size (1)
        0x81, 0x02,       //     Input (Data, Var, Abs)
        0x95, 0x01,       //     Report Count (1)
        0x75, 0x03,       //     Report Size (3)
        0x81, 0x01,       //     Input (Const)
        0x05, 0x01,       //     Usage Page (Generic Desktop)
        0x09, 0x30,       //     Usage (X)
        0x09, 0x31,       //     Usage (Y)
        0x16, 0x01, 0x80, //     Logical Minimum (-32767)
        0x26, 0xFF, 0x7F, //     Logical Maximum (32767)
        0x75, 0x10,       //     Report Size (16)
        0x95, 0x02,       //     Report Count (2)
        0x81, 0x06,       //     Input (Data, Var, Rel)
        0x09, 0x38,       //     Usage (Wheel)
        0x15, 0x81,       //     Logical Minimum (-127)
        0x25, 0x7F,       //     Logical Maximum (127)
        0x75, 0x08,       //     Report Size (8)
        0x95, 0x01,       //     Report Count (1)
        0x81, 0x06,       //     Input (Data, Var, Rel)
        0x05, 0x0C,       //     Usage Page (Consumer)
        0x0A, 0x38, 0x02, //     Usage (AC Pan)
        0x95, 0x01,       //     Report Count (1)
        0x81, 0x06,       //     Input (Data, Var, Rel)
        0xC0,             //   End Collection
        0xC0,             // End Collection
    ];

    public const int MaxDelta = 32767;

    [Flags]
    public enum Buttons : byte { None = 0, Left = 1, Right = 2, Middle = 4 }

    public static byte[] Mouse(int dx, int dy, Buttons buttons = Buttons.None, int wheel = 0, int pan = 0)
    {
        dx = Math.Clamp(dx, -MaxDelta, MaxDelta);
        dy = Math.Clamp(dy, -MaxDelta, MaxDelta);
        return
        [
            (byte)((byte)buttons & 0x1F),
            (byte)dx, (byte)(dx >> 8),
            (byte)dy, (byte)(dy >> 8),
            (byte)(sbyte)Math.Clamp(wheel, -127, 127),
            (byte)(sbyte)Math.Clamp(pan, -127, 127),
        ];
    }

    /// <summary>Boot-compatible keyboard (modifiers, reserved, keys[6]) with key usages 0-255 (LANG1/LANG2 included).</summary>
    public static ReadOnlySpan<byte> KeyboardDescriptor =>
    [
        0x05, 0x01, 0x09, 0x06, 0xA1, 0x01,             // Generic Desktop / Keyboard / Collection (Application)
        0x05, 0x07, 0x19, 0xE0, 0x29, 0xE7,             //   Keyboard page, LeftControl..RightGUI
        0x15, 0x00, 0x25, 0x01, 0x75, 0x01, 0x95, 0x08, //   0..1, 8 x 1 bit
        0x81, 0x02,                                     //   Input (Data, Var, Abs) modifiers
        0x95, 0x01, 0x75, 0x08, 0x81, 0x01,             //   reserved byte
        0x05, 0x08, 0x19, 0x01, 0x29, 0x05,             //   LEDs Num Lock..Kana
        0x95, 0x05, 0x75, 0x01, 0x91, 0x02,             //   Output (Data, Var, Abs)
        0x95, 0x01, 0x75, 0x03, 0x91, 0x01,             //   Output (Const) padding
        0x05, 0x07, 0x19, 0x00, 0x2A, 0xFF, 0x00,       //   Keyboard page 0..255
        0x15, 0x00, 0x26, 0xFF, 0x00, 0x75, 0x08, 0x95, 0x06,
        0x81, 0x00,                                     //   Input (Data, Array)
        0xC0,
    ];

    public static byte[] Keyboard(byte modifiers, params byte[] keys)
    {
        var r = new byte[8];
        r[0] = modifiers;
        for (int i = 0; i < Math.Min(keys.Length, 6); i++) r[2 + i] = keys[i];
        return r;
    }

    // Modifier bits in the keyboard report.
    public const byte Ctrl = 0x01, Shift = 0x02, Alt = 0x04, Win = 0x08, RightCtrl = 0x10, RightAlt = 0x40;

    /// <summary>The Korean/English (한/영) toggle: Right Alt.</summary>
    public static readonly Stroke HangulToggle = new(RightAlt, 0);

    /// <summary>
    /// Why the phone itself takes this stroke instead of the app on screen, or null. Measured on a Galaxy Z Fold7
    /// (One UI 8) with Parsec 2026-12-18: Esc that the app does not use becomes Back (Parsec then ends the remote
    /// session); Alt+F4 closed the phone app; Win+R put another phone app in front. Alt+Tab and Alt+Esc are the
    /// phone's app switcher and Home keys. Android does not let ordinary apps take these.
    /// </summary>
    public static string? TakenByPhone(Stroke s)
    {
        byte alt = Alt | RightAlt;
        if ((s.Modifiers & (Win | 0x80)) != 0) return "Win (Meta) combinations are the phone's own shortcuts";
        if (s.Usage == 0x29) return "Esc acts as Back on the phone when the app does not use it (in Parsec it ends the remote session)";
        if ((s.Modifiers & alt) != 0 && s.Usage == 0x3D) return "Alt+F4 closes the app on the phone";
        if ((s.Modifiers & alt) != 0 && s.Usage == 0x2B) return "Alt+Tab is the phone's app switcher";
        return null;
    }

    /// <summary>One key press: modifier bits plus one key usage (0 for a modifier-only press such as Win).</summary>
    public readonly record struct Stroke(byte Modifiers, byte Usage);

    /// <summary>
    /// US-layout key for a printable ASCII character, or null. The receiving side (the phone, or a remote PC behind a
    /// remote-desktop app) turns key positions into characters with its own layout, so this is exact only with a US
    /// layout there; Korean Windows uses the same positions for ASCII.
    /// </summary>
    public static Stroke? ForChar(char c)
    {
        if (c is >= 'a' and <= 'z') return new(0, (byte)(0x04 + c - 'a'));
        if (c is >= 'A' and <= 'Z') return new(Shift, (byte)(0x04 + c - 'A'));
        if (c is >= '1' and <= '9') return new(0, (byte)(0x1E + c - '1'));
        int i = Unshifted.IndexOf(c);
        if (i >= 0) return new(0, UnshiftedUsages[i]);
        i = Shifted.IndexOf(c);
        if (i >= 0) return new(Shift, ShiftedUsages[i]);
        return null;
    }

    private const string Unshifted = "0\n\t -=[]\\;'`,./";
    private static readonly byte[] UnshiftedUsages = [0x27, 0x28, 0x2B, 0x2C, 0x2D, 0x2E, 0x2F, 0x30, 0x31, 0x33, 0x34, 0x35, 0x36, 0x37, 0x38];
    private const string Shifted = "!@#$%^&*()_+{}|:\"~<>?";
    private static readonly byte[] ShiftedUsages = [0x1E, 0x1F, 0x20, 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x2D, 0x2E, 0x2F, 0x30, 0x31, 0x33, 0x34, 0x35, 0x36, 0x37, 0x38];

    /// <summary>Named keys for key combos (lower case). Letters, digits and single symbols are handled by <see cref="ForChar"/>.</summary>
    public static readonly IReadOnlyDictionary<string, byte> NamedKeys = BuildNamedKeys();

    private static Dictionary<string, byte> BuildNamedKeys()
    {
        var d = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase)
        {
            ["enter"] = 0x28, ["return"] = 0x28, ["esc"] = 0x29, ["escape"] = 0x29, ["backspace"] = 0x2A,
            ["tab"] = 0x2B, ["space"] = 0x2C, ["capslock"] = 0x39, ["printscreen"] = 0x46, ["scrolllock"] = 0x47,
            ["pause"] = 0x48, ["insert"] = 0x49, ["home"] = 0x4A, ["pageup"] = 0x4B, ["delete"] = 0x4C, ["del"] = 0x4C,
            ["end"] = 0x4D, ["pagedown"] = 0x4E, ["right"] = 0x4F, ["left"] = 0x50, ["down"] = 0x51, ["up"] = 0x52,
            ["menu"] = 0x65, ["apps"] = 0x65,
            // LANG1 / LANG2 (the 한/영 and 한자 keys of a Korean USB keyboard). The phone turns LANG1 into KANA, which
            // Parsec did not pass on (measured); "hangul" and "hanja" below are Right Alt / Right Ctrl instead.
            ["lang1"] = 0x90, ["lang2"] = 0x91,
        };
        for (int f = 1; f <= 12; f++) d["f" + f] = (byte)(0x3A + f - 1);
        return d;
    }

    private static readonly Dictionary<string, byte> ModifierNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = Ctrl, ["control"] = Ctrl, ["shift"] = Shift, ["alt"] = Alt,
        ["win"] = Win, ["windows"] = Win, ["meta"] = Win, ["cmd"] = Win, ["super"] = Win,
        ["ralt"] = RightAlt, ["altgr"] = RightAlt, ["rctrl"] = RightCtrl,
        // Korean Windows treats Right Alt as 한/영 and Right Ctrl as 한자 (measured through Parsec: Right Alt toggled
        // the remote PC's IME, LANG1 did not).
        ["hangul"] = RightAlt, ["han_eng"] = RightAlt, ["hanja"] = RightCtrl,
    };

    /// <summary>
    /// Parses a combo such as "ctrl+c", "win+r", "alt+f4", "shift+f10", "esc", "win" into one stroke.
    /// Throws <see cref="PhoneException"/> with the accepted names when a part is unknown.
    /// </summary>
    public static Stroke ParseCombo(string combo)
    {
        var parts = combo.Trim().Split('+', StringSplitOptions.TrimEntries);
        // "ctrl++" → the last part is "+": split leaves two empty strings at the end.
        if (combo.TrimEnd().EndsWith("++", StringComparison.Ordinal)) parts = [.. parts.Where(p => p.Length > 0), "+"];
        byte mods = 0;
        byte? usage = null;
        foreach (var p in parts)
        {
            if (p.Length == 0) throw new PhoneException($"Empty part in key combo \"{combo}\".");
            if (ModifierNames.TryGetValue(p, out byte m)) { mods |= m; continue; }
            if (usage != null) throw new PhoneException($"Key combo \"{combo}\" has more than one non-modifier key; send them one after another.");
            if (NamedKeys.TryGetValue(p, out byte u)) usage = u;
            else if (p.Length == 1 && ForChar(char.ToLowerInvariant(p[0])) is { } s) { usage = s.Usage; mods |= s.Modifiers; }
            else throw new PhoneException($"Unknown key \"{p}\" in \"{combo}\". Use modifiers ctrl, shift, alt, win, and a letter, " +
                                          "digit, symbol or one of: " + string.Join(", ", NamedKeys.Keys));
        }
        return new Stroke(mods, usage ?? 0);
    }

    /// <summary>Keyboard reports for one stroke: modifiers down, key down, key up, modifiers up.</summary>
    public static IEnumerable<byte[]> Press(Stroke s)
    {
        if (s.Modifiers != 0) yield return Keyboard(s.Modifiers);
        if (s.Usage != 0) yield return Keyboard(s.Modifiers, s.Usage);
        if (s.Usage != 0 && s.Modifiers != 0) yield return Keyboard(s.Modifiers);
        yield return Keyboard(0);
    }

    // ---------------- Hangul 2-set (두벌식) ----------------

    private const string Choseong = "ㄱㄲㄴㄷㄸㄹㅁㅂㅃㅅㅆㅇㅈㅉㅊㅋㅌㅍㅎ";
    private const string Jungseong = "ㅏㅐㅑㅒㅓㅔㅕㅖㅗㅘㅙㅚㅛㅜㅝㅞㅟㅠㅡㅢㅣ";
    private static readonly string[] Jongseong =
        ["", "ㄱ", "ㄲ", "ㄳ", "ㄴ", "ㄵ", "ㄶ", "ㄷ", "ㄹ", "ㄺ", "ㄻ", "ㄼ", "ㄽ", "ㄾ", "ㄿ", "ㅀ", "ㅁ", "ㅂ", "ㅄ", "ㅅ", "ㅆ", "ㅇ", "ㅈ", "ㅊ", "ㅋ", "ㅌ", "ㅍ", "ㅎ"];

    /// <summary>Compound jamo typed as two keys.</summary>
    private static readonly Dictionary<char, string> Compound = new()
    {
        ['ㅘ'] = "ㅗㅏ", ['ㅙ'] = "ㅗㅐ", ['ㅚ'] = "ㅗㅣ", ['ㅝ'] = "ㅜㅓ", ['ㅞ'] = "ㅜㅔ", ['ㅟ'] = "ㅜㅣ", ['ㅢ'] = "ㅡㅣ",
        ['ㄳ'] = "ㄱㅅ", ['ㄵ'] = "ㄴㅈ", ['ㄶ'] = "ㄴㅎ", ['ㄺ'] = "ㄹㄱ", ['ㄻ'] = "ㄹㅁ", ['ㄼ'] = "ㄹㅂ", ['ㄽ'] = "ㄹㅅ",
        ['ㄾ'] = "ㄹㅌ", ['ㄿ'] = "ㄹㅍ", ['ㅀ'] = "ㄹㅎ", ['ㅄ'] = "ㅂㅅ",
    };

    /// <summary>Single jamo → the Latin key it sits on in 2-set (lower case; upper case = with Shift).</summary>
    private static readonly Dictionary<char, char> JamoKeys = new()
    {
        ['ㅂ'] = 'q', ['ㅈ'] = 'w', ['ㄷ'] = 'e', ['ㄱ'] = 'r', ['ㅅ'] = 't', ['ㅛ'] = 'y', ['ㅕ'] = 'u', ['ㅑ'] = 'i', ['ㅐ'] = 'o', ['ㅔ'] = 'p',
        ['ㅁ'] = 'a', ['ㄴ'] = 's', ['ㅇ'] = 'd', ['ㄹ'] = 'f', ['ㅎ'] = 'g', ['ㅗ'] = 'h', ['ㅓ'] = 'j', ['ㅏ'] = 'k', ['ㅣ'] = 'l',
        ['ㅋ'] = 'z', ['ㅌ'] = 'x', ['ㅊ'] = 'c', ['ㅍ'] = 'v', ['ㅠ'] = 'b', ['ㅜ'] = 'n', ['ㅡ'] = 'm',
        ['ㅃ'] = 'Q', ['ㅉ'] = 'W', ['ㄸ'] = 'E', ['ㄲ'] = 'R', ['ㅆ'] = 'T', ['ㅒ'] = 'O', ['ㅖ'] = 'P',
    };

    public static bool IsHangul(char c) => c is >= '가' and <= '힣' || JamoKeys.ContainsKey(c) || Compound.ContainsKey(c);

    /// <summary>
    /// The Latin keys that type <paramref name="text"/> on a 2-set Korean IME in Korean mode ("한글" → "gksrmf").
    /// Non-Hangul characters are passed through unchanged. The IME composes the syllables itself.
    /// </summary>
    public static string HangulToKeys(string text)
    {
        var sb = new StringBuilder();
        foreach (char c in text)
        {
            if (c is >= '가' and <= '힣')
            {
                int s = c - 0xAC00;
                AppendJamo(sb, Choseong[s / (21 * 28)]);
                AppendJamo(sb, Jungseong[s / 28 % 21]);
                if (Jongseong[s % 28] is { Length: 1 } jong) AppendJamo(sb, jong[0]);
            }
            else if (JamoKeys.ContainsKey(c) || Compound.ContainsKey(c)) AppendJamo(sb, c);
            else sb.Append(c);
        }
        return sb.ToString();
    }

    private static void AppendJamo(StringBuilder sb, char jamo)
    {
        if (Compound.TryGetValue(jamo, out var parts)) foreach (char p in parts) sb.Append(JamoKeys[p]);
        else sb.Append(JamoKeys[jamo]);
    }

    /// <summary>
    /// Splits text into runs typed in one language mode: (true, keys) for Hangul runs, (false, text) for the rest.
    /// Spaces and punctuation stay in the run they are in, so "안녕 하세요" is one Korean run.
    /// </summary>
    public static List<(bool Korean, string Text, string Keys)> Runs(string text)
    {
        var runs = new List<(bool, string, string)>();
        var cur = new StringBuilder();
        bool? korean = null;
        foreach (char c in text)
        {
            bool? k = IsHangul(c) ? true : c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' ? false : null; // neutral: digits, spaces, symbols
            if (k != null && korean != null && k != korean)
            {
                runs.Add((korean.Value, cur.ToString(), korean.Value ? HangulToKeys(cur.ToString()) : cur.ToString()));
                cur.Clear();
            }
            if (k != null) korean = k;
            cur.Append(c);
        }
        if (cur.Length > 0) runs.Add((korean ?? false, cur.ToString(), korean == true ? HangulToKeys(cur.ToString()) : cur.ToString()));
        return runs;
    }
}
