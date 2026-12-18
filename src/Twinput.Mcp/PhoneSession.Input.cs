using Step = Twinput.Mcp.ScrcpyChannel.InputStep;

namespace Twinput.Mcp;

/// <summary>
/// Hardware-like mouse and keyboard (UHID through the scrcpy server) for apps that ignore touch, shell input and
/// paste, such as remote-desktop clients (Parsec forwards only events from a real input device; measured 2026-12-18:
/// `input mouse scroll` did nothing there, a UHID wheel scrolled the remote PC).
/// The mouse is relative, so it is placed with a closed loop: push it into the top-left corner, move, read the cursor
/// position back from `dumpsys input`, correct. Main display only: hardware input goes to the user's screen.
/// </summary>
public sealed partial class PhoneSession
{
    internal const string MouseName = "Twinput AI mouse";

    /// <summary>Screen pixels per mouse count, measured on the phone (2.68 on the Fold7 with acceleration off).</summary>
    private double _mouseGain;

    /// <summary>How close the cursor must get to the target (screen px).</summary>
    private const double MouseTolerance = 4;

    private async Task<ScrcpyChannel> InputChannelAsync(Target t, CancellationToken ct)
    {
        if (t.Virtual)
            throw new PhoneException("Mouse and keyboard input works on the main screen only (a hardware mouse and keyboard act on the user's screen). Use display \"main\".");
        return await TextChannelAsync(t, ct).ConfigureAwait(false);
    }

    private async Task<PhoneParsers.PointerInfo?> PointerAsync(CancellationToken ct)
        => PhoneParsers.ParsePointer(await _adb.ShellAsync(PointerCommand, ct, 1.5, "mouse position").ConfigureAwait(false), MouseName);

    private static IEnumerable<Step> MoveSteps(double dx, double dy, HidInput.Buttons buttons = HidInput.Buttons.None, int pauseMs = 0)
    {
        long cx = (long)Math.Round(dx), cy = (long)Math.Round(dy);
        do
        {
            int sx = (int)Math.Clamp(cx, -HidInput.MaxDelta, HidInput.MaxDelta);
            int sy = (int)Math.Clamp(cy, -HidInput.MaxDelta, HidInput.MaxDelta);
            yield return new Step(HidInput.MouseId, HidInput.Mouse(sx, sy, buttons), pauseMs);
            cx -= sx; cy -= sy;
        } while (cx != 0 || cy != 0);
    }

    /// <summary>
    /// Moves the cursor to (x, y) in screen pixels and returns where it ended up. With <paramref name="fromCorner"/>
    /// it first pushes the cursor into the top-left corner (a known start); otherwise it starts from where it is.
    /// </summary>
    private async Task<(double X, double Y)> MoveMouseAsync(ScrcpyChannel ch, int x, int y, CancellationToken ct,
        HidInput.Buttons held = HidInput.Buttons.None, bool fromCorner = true)
    {
        double px = 0, py = 0;
        if (fromCorner)
            await ch.InputAsync([new(HidInput.MouseId, HidInput.Mouse(-HidInput.MaxDelta, -HidInput.MaxDelta, held), 20),
                                 new(HidInput.MouseId, HidInput.Mouse(-HidInput.MaxDelta, -HidInput.MaxDelta, held), 30)], ct).ConfigureAwait(false);
        else if (await PointerAsync(ct).ConfigureAwait(false) is { } now) (px, py) = (now.X, now.Y);

        if (_mouseGain <= 0)
        {
            // Measure the gain with a move small enough not to hit the far edge (gain up to ~15 px per count).
            const int probe = 100;
            await ch.InputAsync([.. MoveSteps(probe, probe, held, 40)], ct).ConfigureAwait(false);
            var p = await PointerAsync(ct).ConfigureAwait(false)
                ?? throw new PhoneException("The phone did not report the mouse cursor position, so the mouse cannot be placed.");
            double g = ((p.X - px) + (p.Y - py)) / (2.0 * probe);
            _mouseGain = g > 0.2 ? g : 1;
            (px, py) = (p.X, p.Y);
        }

        for (int round = 0; round < 4; round++)
        {
            double ex = x - px, ey = y - py;
            if (Math.Abs(ex) <= MouseTolerance && Math.Abs(ey) <= MouseTolerance) break;
            if (round > 0 && !Budget.Has(TimeSpan.FromSeconds(1.5))) break;
            await ch.InputAsync([.. MoveSteps(ex / _mouseGain, ey / _mouseGain, held, 40)], ct).ConfigureAwait(false);
            if (await PointerAsync(ct).ConfigureAwait(false) is not { } p) break;
            // Learn the gain from the larger axis move (pointer acceleration makes big moves go further).
            double moved = Math.Abs(ex) >= Math.Abs(ey) ? (p.X - px) / (ex / _mouseGain) : (p.Y - py) / (ey / _mouseGain);
            if (Math.Max(Math.Abs(ex), Math.Abs(ey)) > 30 && moved > 0.2 && double.IsFinite(moved)) _mouseGain = moved;
            (px, py) = (p.X, p.Y);
        }
        return (px, py);
    }

    private static string Off((double X, double Y) at, int x, int y)
        => Math.Abs(at.X - x) > MouseTolerance * 3 || Math.Abs(at.Y - y) > MouseTolerance * 3
            ? $" The cursor ended at ({at.X:F0},{at.Y:F0}) device px instead of ({x},{y})."
            : "";

    public Task<PhoneResult> MouseMoveAsync(int? index, double? x, double? y, bool includeImage, CancellationToken ct)
        => ActAsync("main", includeImage, false, ct, async (t, s) =>
        {
            var ch = await InputChannelAsync(t, ct).ConfigureAwait(false);
            var (dx, dy) = Resolve(s, index, x, y);
            var at = await MoveMouseAsync(ch, dx, dy, ct).ConfigureAwait(false);
            return $"Moved the mouse to {Where(s, index, dx, dy)}.{Off(at, dx, dy)}";
        });

    public Task<PhoneResult> MouseClickAsync(int? index, double? x, double? y, string button, int clicks, bool includeImage, CancellationToken ct)
        => ActAsync("main", includeImage, false, ct, async (t, s) =>
        {
            var b = ParseButton(button);
            clicks = Math.Clamp(clicks, 1, 3);
            var ch = await InputChannelAsync(t, ct).ConfigureAwait(false);
            var (dx, dy) = Resolve(s, index, x, y);
            var at = await MoveMouseAsync(ch, dx, dy, ct).ConfigureAwait(false);
            var steps = new List<Step>();
            for (int i = 0; i < clicks; i++)
            {
                steps.Add(new(HidInput.MouseId, HidInput.Mouse(0, 0, b), 40));
                steps.Add(new(HidInput.MouseId, HidInput.Mouse(0, 0), i < clicks - 1 ? 60 : 0));
            }
            await ch.InputAsync(steps, ct).ConfigureAwait(false);
            string what = clicks switch { 2 => "Double-clicked", 3 => "Triple-clicked", _ => "Clicked" };
            return $"{what} the {button.ToLowerInvariant()} mouse button at {Where(s, index, dx, dy)}.{Off(at, dx, dy)}";
        });

    public Task<PhoneResult> MouseDragAsync(double x1, double y1, double x2, double y2, string button, bool includeImage, CancellationToken ct)
        => ActAsync("main", includeImage, false, ct, async (t, s) =>
        {
            var b = ParseButton(button);
            var ch = await InputChannelAsync(t, ct).ConfigureAwait(false);
            var (ax, ay) = Resolve(s, null, x1, y1);
            var (bx, by) = Resolve(s, null, x2, y2);
            var start = await MoveMouseAsync(ch, ax, ay, ct).ConfigureAwait(false);
            bool released = false;
            await ch.InputAsync([new(HidInput.MouseId, HidInput.Mouse(0, 0, b), 80)], ct).ConfigureAwait(false);
            try
            {
                // While a button is held the phone reports no cursor position (touchingPointers has none), so the move
                // is open-loop with the measured gain, in steps so the app sees a drag.
                await ch.InputAsync([.. DragSteps(bx - start.X, by - start.Y, _mouseGain, b)], ct).ConfigureAwait(false);
                await ch.InputAsync([new(HidInput.MouseId, HidInput.Mouse(0, 0), 0)], ct).ConfigureAwait(false);
                released = true;
                var end = Budget.Has(TimeSpan.FromSeconds(1.2)) && await PointerAsync(ct).ConfigureAwait(false) is { } p ? (p.X, p.Y) : (bx, by);
                return $"Dragged with the {button.ToLowerInvariant()} mouse button from ({x1:F0},{y1:F0}) to ({x2:F0},{y2:F0}).{Off(end, bx, by)}";
            }
            finally
            {
                // Always let go of the button, even when the budget ran out mid-drag.
                if (!released)
                    try { await ch.InputAsync([new(HidInput.MouseId, HidInput.Mouse(0, 0))], CancellationToken.None).ConfigureAwait(false); }
                    catch (Exception e) { Log("releasing the mouse button failed: " + e.Message); }
            }
        });

    /// <summary>
    /// A drag of (dx, dy) screen px as 12 mouse reports with the button held; the counts are rounded cumulatively so
    /// the parts add up to the whole move.
    /// </summary>
    internal static IEnumerable<Step> DragSteps(double dx, double dy, double gain, HidInput.Buttons held, int parts = 12)
    {
        double tx = dx / gain, ty = dy / gain;
        int sentX = 0, sentY = 0;
        for (int i = 1; i <= parts; i++)
        {
            int cx = (int)Math.Round(tx * i / parts) - sentX, cy = (int)Math.Round(ty * i / parts) - sentY;
            sentX += cx; sentY += cy;
            yield return new Step(HidInput.MouseId, HidInput.Mouse(cx, cy, held), 25);
        }
        yield return new Step(HidInput.MouseId, HidInput.Mouse(0, 0, held), 80); // hold still before letting go
    }

    public Task<PhoneResult> MouseScrollAsync(int? index, double? x, double? y, string direction, int ticks, bool includeImage, CancellationToken ct)
        => ActAsync("main", includeImage, false, ct, async (t, s) =>
        {
            ticks = Math.Clamp(ticks, 1, 30);
            var (wheel, pan) = direction.Trim().ToLowerInvariant() switch
            {
                "down" => (-1, 0), "up" => (1, 0), "right" => (0, 1), "left" => (0, -1),
                _ => throw new PhoneException("direction must be up, down, left or right."),
            };
            var ch = await InputChannelAsync(t, ct).ConfigureAwait(false);
            int dx, dy;
            if (index != null || (x != null && y != null)) (dx, dy) = Resolve(s, index, x, y);
            else (dx, dy) = (s.DeviceWidth / 2, s.DeviceHeight / 2);
            var at = await MoveMouseAsync(ch, dx, dy, ct).ConfigureAwait(false);
            var steps = Enumerable.Range(0, ticks).Select(_ => new Step(HidInput.MouseId, HidInput.Mouse(0, 0, wheel: wheel, pan: pan), 30)).ToList();
            await ch.InputAsync(steps, ct).ConfigureAwait(false);
            await Budget.Delay(150, ct).ConfigureAwait(false); // let the content settle before looking
            return $"Scrolled the mouse wheel {direction.ToLowerInvariant()} {ticks} tick{(ticks > 1 ? "s" : "")} at {Where(s, index, dx, dy)}.{Off(at, dx, dy)}";
        });

    public Task<PhoneResult> KeyComboAsync(string keys, int repeat, bool allowPhoneShortcuts, bool includeImage, CancellationToken ct)
    {
        // Parse first, so a typo is an error before anything is sent.
        var parts = keys.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var strokes = parts.Select(HidInput.ParseCombo).ToList();
        if (strokes.Count == 0) throw new PhoneException("Give a key combo such as \"ctrl+c\", \"ctrl+l\" or \"shift+f10\".");
        if (!allowPhoneShortcuts)
            for (int i = 0; i < strokes.Count; i++)
                if (HidInput.TakenByPhone(strokes[i]) is string why)
                    throw new PhoneException($"Not sent: \"{parts[i]}\" would act on the phone, not on the app: {why}. " + PhoneShortcutHelp);
        return ActAsync("main", includeImage, false, ct, async (t, s) =>
        {
            repeat = Math.Clamp(repeat, 1, 20);
            var ch = await InputChannelAsync(t, ct).ConfigureAwait(false);
            var steps = new List<Step>();
            for (int r = 0; r < repeat; r++)
                foreach (var st in strokes)
                    steps.AddRange(HidInput.Press(st).Select(rep => new Step(HidInput.KeyboardId, rep, 25)));
            await ch.InputAsync(steps, ct).ConfigureAwait(false);
            await Budget.Delay(200, ct).ConfigureAwait(false); // a window or menu opening
            return $"Pressed {keys.Trim()}{(repeat > 1 ? $" ×{repeat}" : "")} on the hardware keyboard.";
        });
    }

    internal const string PhoneShortcutHelp =
        "For a remote PC use the mouse instead (the window's X or Cancel button, the taskbar, a click outside a menu), " +
        "or the Explorer address bar (ctrl+l, then type with phone_type mode \"keys\" and submit): " +
        "\"ms-settings:\" pages for Settings, shell:::{2559a1f3-21d7-11d4-bdaf-00c04f60b9f0} for the Run box. " +
        "Pass allow_phone_shortcuts only when the phone's own behaviour is wanted.";

    /// <summary>
    /// Types with the hardware keyboard: one key press per character (US key positions). Hangul is typed as 2-set
    /// (두벌식) key positions, which the receiving IME must be in Korean mode for; with <paramref name="toggleHangul"/>
    /// the Korean/English key is pressed around each Hangul run (assumes English mode at the start).
    /// Returns what was typed; stops early (and says so) when the time budget runs short.
    /// </summary>
    internal async Task<string> TypeKeysAsync(ScrcpyChannel ch, string text, bool toggleHangul, CancellationToken ct)
    {
        foreach (char c in text)
            if (!HidInput.IsHangul(c) && HidInput.ForChar(c) == null && c != '\r')
                throw new PhoneException($"Character '{c}' (U+{(int)c:X4}) cannot be typed as a key press. Use mode \"paste\" for it, or leave it out.");
        int typed = 0;
        foreach (var (korean, part, _) in HidInput.Runs(text.Replace("\r", "")))
        {
            if (korean && toggleHangul) await PressAsync(HidInput.HangulToggle).ConfigureAwait(false);
            try
            {
                // Chunks, so a long text stops cleanly at the budget instead of being cut mid-key.
                foreach (var chunk in part.Chunk(12).Select(c => new string(c)))
                {
                    string keys = korean ? HidInput.HangulToKeys(chunk) : chunk;
                    if (!Budget.Has(TimeSpan.FromMilliseconds(900 + keys.Length * 50)))
                        return $"only the first {typed} of {text.Length} characters (time ran out; type the rest in another call)";
                    var steps = keys.SelectMany(c => HidInput.Press(HidInput.ForChar(c)!.Value)).Select(r => new Step(HidInput.KeyboardId, r, 12)).ToList();
                    await ch.InputAsync(steps, ct).ConfigureAwait(false);
                    typed += chunk.Length;
                }
            }
            finally
            {
                if (korean && toggleHangul) await PressAsync(HidInput.HangulToggle).ConfigureAwait(false);
            }
        }
        return "hardware key presses";

        Task PressAsync(HidInput.Stroke st)
            => ch.InputAsync([.. HidInput.Press(st).Select(r => new Step(HidInput.KeyboardId, r, 30))], ct);
    }

    private static HidInput.Buttons ParseButton(string button) => button.Trim().ToLowerInvariant() switch
    {
        "left" => HidInput.Buttons.Left,
        "right" => HidInput.Buttons.Right,
        "middle" => HidInput.Buttons.Middle,
        _ => throw new PhoneException("button must be left, right or middle."),
    };
}
