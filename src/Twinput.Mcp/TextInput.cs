namespace Twinput.Mcp;

/// <summary>
/// Pure helpers for phone_type: clearing a field, and checking afterwards that the field really shows the text.
/// The check exists because key-event typing once produced "ㅕ뉴 ㅁ 새 ㅊ" for "USB A to C" (Korean keyboard layout)
/// while the tool reported success; typing now always pastes, and a mismatch is reported instead of hidden.
/// </summary>
internal static class TextInput
{
    /// <summary>Ctrl+A selects all in a text field; with nothing to type, a delete empties it.</summary>
    public static string ClearCommand(string input, bool deleteSelection)
        => $"{input}keycombination KEYCODE_CTRL_LEFT KEYCODE_A" + (deleteSelection ? $"; {input}keyevent KEYCODE_DEL" : "");

    /// <summary>
    /// A warning when the focused text field does not show what was typed, or null when it does (or when there is no
    /// field to check). With <paramref name="clear"/>, the field must hold exactly the text.
    /// </summary>
    public static string? Check(IReadOnlyList<UiNode> items, string typed, bool clear)
    {
        var field = items.FirstOrDefault(n => n.Editable && n.Focused) ?? items.FirstOrDefault(n => n.Focused && n.Text.Length > 0);
        if (field == null)
            // Measured: a search box that shows text but is not focused ignores paste and delete alike, and the tool
            // then looked successful. Say so when a text field is on screen but none has focus.
            return items.Any(n => n.Editable)
                ? "Check: no text field has input focus, so the text (or delete) probably went nowhere. Tap the field " +
                  "itself first (or pass its number as index), then type again."
                : null;
        string shown = Normalize(field.Text);
        string want = Normalize(typed);
        if (want.Length == 0 && !clear) return null;
        bool ok = clear ? shown == want || (want.Length == 0 && shown.Length == 0) : shown.Contains(want, StringComparison.Ordinal);
        if (ok) return null;
        if (want.Length == 0 && field.Text.Length > 0 && field.Text != typed)
            return null; // an empty field usually shows its hint text; nothing reliable to compare
        string display = field.Text.Length > 80 ? field.Text[..80] + "…" : field.Text;
        return $"Check: the focused field shows \"{display}\", which does not match what was typed. " +
               "Do not assume the text went in; look at the field (password fields show dots) and tell the user if it is wrong.";
    }

    private static string Normalize(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
