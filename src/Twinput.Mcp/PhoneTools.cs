using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Twinput.Mcp;

/// <summary>The MCP tools. Each wraps a PhoneSession call and turns PhoneException into an error result.</summary>
[McpServerToolType]
public sealed class PhoneTools
{
    internal const string Confirm =
        " Before anything hard to undo (sending a message, deleting, paying, purchasing, changing a setting, calling), " +
        "tell the user exactly what you are about to do and wait for their confirmation.";

    private const string DisplayParam =
        "Where to act: \"main\" (the screen the user sees, default) or \"virtual\" (a hidden screen only you use, only " +
        "when the user asks for work in the background). Omit to keep the display used last.";

    private const string ImageParam = "Also return a screenshot of the result (default false; the element list is returned anyway).";

    public const string Instructions =
        "These tools operate the user's real Android phone over USB, on the screen the user sees: the user watches you " +
        "open apps and press buttons as if they were doing it themselves. Use display \"virtual\" (a hidden screen) only " +
        "when the user asks for the work to happen in the background. Every action returns the updated element list; read it first and ask for an image " +
        "(include_image or phone_screen) only when the list is not enough, e.g. no elements or a picture matters. " +
        "Prefer element numbers over coordinates; coordinates are screenshot pixels. Use phone_open_settings for " +
        "settings screens and phone_open_app to start apps. After working on the hidden screen, call " +
        "phone_show_to_user when the user should see the result." + Confirm +
        " Every call answers within 5 seconds with whatever it had by then; a note says what timed out (for example " +
        "the element list while a menu or animation keeps the screen busy) and a screenshot is included instead. " +
        "For status questions (battery, charging, Wi-Fi, Bluetooth, airplane mode, volume, screen) answer from " +
        "phone_status instead of opening screens. When an app opens with the user's own dialog, tab or unfinished work " +
        "on it, do not close or dismiss it; work in a new tab or a new screen where you can, or ask the user. " +
        "If a result says the lock screen asks for a PIN, pattern or password, tell the user; never enter one. " +
        "If the screen did not change after an " +
        "action, do not repeat the same action; tell the user what you tried and what you see. " +
        "At the end, report what you did and what the screen showed.";

    private readonly PhoneSession _phone;

    public PhoneTools(PhoneSession phone) => _phone = phone;

    /// <summary>
    /// Runs a tool within the 5-second budget. Every step inside is capped by the budget; as a last line of defence,
    /// a call that is still running shortly after the limit is answered anyway (its steps get cancelled and their
    /// adb processes killed in the background).
    /// </summary>
    internal static async Task<CallToolResult> Run(Func<Task<PhoneResult>> body, CancellationToken ct = default,
        [System.Runtime.CompilerServices.CallerMemberName] string tool = "")
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        CallLog.Start(tool); // a start without an end in the log shows a call that never finished
        try
        {
            var result = await RunCore(body, ct).ConfigureAwait(false);
            CallLog.Write(tool, watch.Elapsed, result);
            return result;
        }
        catch (OperationCanceledException)
        {
            CallLog.Line(tool, watch.Elapsed, "CANCELLED by the client");
            throw;
        }
    }

    private static async Task<CallToolResult> RunCore(Func<Task<PhoneResult>> body, CancellationToken ct)
    {
        using var budget = Budget.Start(Budget.ToolLimit, ct);
        try
        {
            var work = body();
            var backstop = Task.Delay(Budget.ToolLimit + TimeSpan.FromMilliseconds(300), CancellationToken.None);
            if (await Task.WhenAny(work, backstop).ConfigureAwait(false) != work)
            {
                _ = work.ContinueWith(t => PhoneSession.Log("late tool result dropped: " + t.Exception?.GetBaseException().Message),
                    TaskContinuationOptions.OnlyOnFaulted);
                return Error($"The phone did not answer within 5 s. Check the screen with phone_screen; do not repeat the action blindly.");
            }
            var r = await work.ConfigureAwait(false);
            var content = new List<ContentBlock> { new TextContentBlock { Text = r.Text } };
            if (r.Jpeg != null) content.Add(ImageContentBlock.FromBytes(r.Jpeg, "image/jpeg"));
            return new CallToolResult { Content = content };
        }
        catch (PhoneException e)
        {
            return Error(e.Message);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Error($"The call ran out of its 5 s. Check the screen with phone_screen; do not repeat the action blindly.");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            PhoneSession.Log("tool error: " + e);
            return Error("Unexpected error: " + e.Message);
        }
    }

    private static CallToolResult Error(string text) => new() { Content = [new TextContentBlock { Text = text }], IsError = true };

    [McpServerTool(Name = "phone_screen", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Look at a display: numbered element list (text, description, id, flags, center point), foreground app " +
                 "and screen size, plus a screenshot (JPEG, longer side about 1000 px) unless image is false. " +
                 "Actions already return the element list, so call this mainly for an image or to switch display.")]
    public Task<CallToolResult> PhoneScreen(
        [Description(DisplayParam)] string? display = null,
        [Description("Include the screenshot (default true). False gives the element list only.")] bool image = true,
        [Description("Include the element list (default true).")] bool elements = true,
        CancellationToken ct = default)
        => Run(() => _phone.ScreenAsync(display, image, elements, ct), ct);

    [McpServerTool(Name = "phone_tap", Destructive = true, OpenWorld = true)]
    [Description("Tap an element by number from the latest element list, or a point in screenshot pixels. Returns the new element list." + Confirm)]
    public Task<CallToolResult> PhoneTap(
        [Description("Element number [n].")] int? index = null,
        [Description("X in screenshot pixels (with y, instead of index).")] double? x = null,
        [Description("Y in screenshot pixels.")] double? y = null,
        [Description(DisplayParam)] string? display = null,
        [Description(ImageParam)] bool include_image = false,
        CancellationToken ct = default)
        => Run(() => _phone.TapAsync(index, x, y, display, include_image, ct), ct);

    [McpServerTool(Name = "phone_long_press", Destructive = true, OpenWorld = true)]
    [Description("Long-press an element or point, e.g. to open a context menu. Returns the new element list." + Confirm)]
    public Task<CallToolResult> PhoneLongPress(
        [Description("Element number [n].")] int? index = null,
        [Description("X in screenshot pixels.")] double? x = null,
        [Description("Y in screenshot pixels.")] double? y = null,
        [Description("Press duration in milliseconds (default 800).")] int durationMs = 800,
        [Description(DisplayParam)] string? display = null,
        [Description(ImageParam)] bool include_image = false,
        CancellationToken ct = default)
        => Run(() => _phone.LongPressAsync(index, x, y, durationMs, display, include_image, ct), ct);

    [McpServerTool(Name = "phone_swipe", Destructive = true, OpenWorld = true)]
    [Description("Swipe from one point to another (screenshot pixels). Returns the new element list.")]
    public Task<CallToolResult> PhoneSwipe(
        [Description("Start X.")] double x1, [Description("Start Y.")] double y1,
        [Description("End X.")] double x2, [Description("End Y.")] double y2,
        [Description("Duration in milliseconds (default 300).")] int durationMs = 300,
        [Description(DisplayParam)] string? display = null,
        [Description(ImageParam)] bool include_image = false,
        CancellationToken ct = default)
        => Run(() => _phone.SwipeAsync(x1, y1, x2, y2, durationMs, display, include_image, ct), ct);

    [McpServerTool(Name = "phone_scroll", Destructive = false, OpenWorld = true)]
    [Description("Scroll the content: 'down' shows what is further down, also 'up', 'left', 'right'. Returns the new element list.")]
    public Task<CallToolResult> PhoneScroll(
        [Description("up, down, left or right.")] string direction,
        [Description("How far, as a share of the screen (0.1-0.9, default 0.5).")] double amount = 0.5,
        [Description("Optional element number of the scrollable area to scroll inside.")] int? index = null,
        [Description(DisplayParam)] string? display = null,
        [Description(ImageParam)] bool include_image = false,
        CancellationToken ct = default)
        => Run(() => _phone.ScrollAsync(direction, amount, index, display, include_image, ct), ct);

    [McpServerTool(Name = "phone_type", Destructive = true, OpenWorld = true)]
    [Description("Type text into the focused field. mode \"paste\" (default): exactly as given, whatever keyboard " +
                 "language is active; all text (Korean, English, emoji) is pasted through the phone clipboard, which is " +
                 "restored afterwards (the phone may briefly show a 'copied' message). mode \"keys\": presses keys on a " +
                 "hardware keyboard (US key positions; main screen only), for apps that ignore paste such as remote-desktop " +
                 "apps (Parsec): letters, digits, symbols, Enter, Tab and Hangul (typed as 2-set key positions, so the " +
                 "receiving side must be in Korean input mode; hangul_toggle presses the Korean/English key (Right Alt, " +
                 "as on Korean Windows) around Korean parts, assuming English mode at the start). clear replaces what the field holds. Optionally tap an element " +
                 "first and press Enter after; in chat apps Enter may send the message. The result warns when the field " +
                 "does not show the typed text." + Confirm)]
    public Task<CallToolResult> PhoneType(
        [Description("The text to type.")] string text,
        [Description("Press Enter after typing (default false).")] bool submit = false,
        [Description("Optional element number to tap (focus) before typing.")] int? index = null,
        [Description("Replace the field's current text (select all first). With an empty text, just empty the field.")] bool clear = false,
        [Description("\"paste\" (default) or \"keys\" (hardware key presses).")] string mode = "paste",
        [Description("mode keys only: press the Korean/English key before and after each Korean part (default false).")] bool hangul_toggle = false,
        [Description(DisplayParam)] string? display = null,
        [Description(ImageParam)] bool include_image = false,
        CancellationToken ct = default)
        => Run(() => _phone.TypeAsync(text, submit, index, display, include_image, ct, clear, mode, hangul_toggle), ct);

    [McpServerTool(Name = "phone_do", Destructive = true, OpenWorld = true)]
    [Description("Do several steps in one call, then wait until the screen stops changing and return the element list " +
                 "once (no list between steps). Faster than one call per step when you already know the steps, e.g. " +
                 "[\"tap id:search_plate\", \"type battery\", \"key enter\"]. Steps: \"tap <n>\" (element number from the " +
                 "latest result), \"tap <x> <y>\" (screenshot pixels), \"tap text:<text>\" or \"tap id:<resource id>\" " +
                 "(looked up on the screen as it is at that step, so use these after a step that changes the screen), " +
                 "\"type <text>\" (pasted into the focused field), \"key <name>\" or just \"back\", \"home\", \"enter\", " +
                 "\"scroll up|down|left|right\", \"wait <ms>\" (up to 2000). At most 12 steps. When a step fails, or the " +
                 "5-second time runs out, the call stops there, says which step and which were not done, and shows the " +
                 "screen as it is." + Confirm)]
    public Task<CallToolResult> PhoneDo(
        [Description("The steps, in order, e.g. [\"tap text:Search\", \"type battery\"].")] string[] steps,
        [Description(DisplayParam)] string? display = null,
        [Description(ImageParam)] bool include_image = false,
        CancellationToken ct = default)
        => Run(() => _phone.DoAsync(steps, display, include_image, ct), ct);

    [McpServerTool(Name = "phone_key_combo", Destructive = true, OpenWorld = true)]
    [Description("Press a key or key combination on a hardware keyboard (main screen), e.g. for a remote-desktop app " +
                 "(Parsec) or a PC-style app: \"ctrl+c\", \"ctrl+v\", \"ctrl+a\", \"ctrl+l\", \"shift+f10\", \"up\", " +
                 "\"f5\", \"hangul\" (Korean/English key: Right Alt). Several combos in a row are separated by commas: " +
                 "\"ctrl+a, delete\". Modifiers: ctrl, shift, alt, win, ralt, rctrl. Keys: letters, digits, symbols, enter, " +
                 "esc, tab, space, backspace, delete, insert, home, end, pageup, pagedown, up, down, left, right, f1-f12, " +
                 "menu, capslock, printscreen, hangul, hanja. The phone keeps some keys for itself and they never reach the " +
                 "app: Esc (Back; in Parsec it ends the remote session), Win combinations, Alt+Tab, Alt+F4. These are " +
                 "refused unless allow_phone_shortcuts is set; for a remote PC use the mouse or the Explorer address bar " +
                 "instead. Returns the new element list." + Confirm)]
    public Task<CallToolResult> PhoneKeyCombo(
        [Description("Key combo, e.g. \"ctrl+l\"; several separated by commas.")] string keys,
        [Description("How many times (1-20, default 1).")] int repeat = 1,
        [Description("Send Esc, Win, Alt+Tab or Alt+F4 anyway, for the phone's own behaviour (default false).")] bool allow_phone_shortcuts = false,
        [Description(ImageParam)] bool include_image = false,
        CancellationToken ct = default)
        => Run(() => _phone.KeyComboAsync(keys, repeat, allow_phone_shortcuts, include_image, ct), ct);

    private const string MouseNote =
        " Uses a hardware mouse on the main screen, which remote-desktop apps (Parsec) pass on to the remote PC; " +
        "prefer phone_tap/phone_scroll for ordinary phone apps.";

    [McpServerTool(Name = "phone_mouse_scroll", Destructive = false, OpenWorld = true)]
    [Description("Turn the mouse wheel at an element or point (default: the middle of the screen). 'down' shows what " +
                 "is further down; 'left'/'right' scroll sideways. Returns the new element list." + MouseNote)]
    public Task<CallToolResult> PhoneMouseScroll(
        [Description("up, down, left or right.")] string direction,
        [Description("Wheel ticks (1-30, default 3).")] int ticks = 3,
        [Description("Element number [n] to scroll over.")] int? index = null,
        [Description("X in screenshot pixels.")] double? x = null,
        [Description("Y in screenshot pixels.")] double? y = null,
        [Description(ImageParam)] bool include_image = false,
        CancellationToken ct = default)
        => Run(() => _phone.MouseScrollAsync(index, x, y, direction, ticks, include_image, ct), ct);

    [McpServerTool(Name = "phone_mouse_click", Destructive = true, OpenWorld = true)]
    [Description("Click a mouse button at an element or point: button \"right\" opens a context menu, clicks 2 is a " +
                 "double click. Returns the new element list." + MouseNote + Confirm)]
    public Task<CallToolResult> PhoneMouseClick(
        [Description("Element number [n].")] int? index = null,
        [Description("X in screenshot pixels.")] double? x = null,
        [Description("Y in screenshot pixels.")] double? y = null,
        [Description("left (default), right or middle.")] string button = "left",
        [Description("1 (default), 2 for a double click, 3 for a triple click.")] int clicks = 1,
        [Description(ImageParam)] bool include_image = false,
        CancellationToken ct = default)
        => Run(() => _phone.MouseClickAsync(index, x, y, button, clicks, include_image, ct), ct);

    [McpServerTool(Name = "phone_mouse_drag", Destructive = true, OpenWorld = true)]
    [Description("Hold a mouse button and drag from one point to another (screenshot pixels), e.g. a scroll bar, a " +
                 "window or a text selection. Returns the new element list." + MouseNote + Confirm)]
    public Task<CallToolResult> PhoneMouseDrag(
        [Description("Start X.")] double x1, [Description("Start Y.")] double y1,
        [Description("End X.")] double x2, [Description("End Y.")] double y2,
        [Description("left (default), right or middle.")] string button = "left",
        [Description(ImageParam)] bool include_image = false,
        CancellationToken ct = default)
        => Run(() => _phone.MouseDragAsync(x1, y1, x2, y2, button, include_image, ct), ct);

    [McpServerTool(Name = "phone_mouse_move", Destructive = false, OpenWorld = true)]
    [Description("Move the mouse pointer to an element or point without clicking (hover), e.g. to show a tooltip or " +
                 "a hidden toolbar. Returns the new element list." + MouseNote)]
    public Task<CallToolResult> PhoneMouseMove(
        [Description("Element number [n].")] int? index = null,
        [Description("X in screenshot pixels.")] double? x = null,
        [Description("Y in screenshot pixels.")] double? y = null,
        [Description(ImageParam)] bool include_image = false,
        CancellationToken ct = default)
        => Run(() => _phone.MouseMoveAsync(index, x, y, include_image, ct), ct);

    [McpServerTool(Name = "phone_key", Destructive = false, OpenWorld = true)]
    [Description("Press a key: back, home, recents, enter, delete (backspace: removes the character before the cursor; " +
                 "to empty a field use phone_type with clear), tab (on the chosen display); wake, sleep, power, " +
                 "volume_up, volume_down, mute, notifications (whole phone). Returns the new element list.")]
    public Task<CallToolResult> PhoneKey(
        [Description("Key name.")] string key,
        [Description("How many times (1-20, default 1).")] int repeat = 1,
        [Description(DisplayParam)] string? display = null,
        [Description(ImageParam)] bool include_image = false,
        CancellationToken ct = default)
        => Run(() => _phone.KeyAsync(key, repeat, display, include_image, ct), ct);

    [McpServerTool(Name = "phone_open_app", Destructive = false, OpenWorld = true)]
    [Description("Start an app by its label as shown on the phone (e.g. '카카오톡', 'Settings') or by package name. Returns its element list.")]
    public Task<CallToolResult> PhoneOpenApp(
        [Description("App label or package name.")] string app,
        [Description(DisplayParam)] string? display = null,
        [Description(ImageParam)] bool include_image = false,
        CancellationToken ct = default)
        => Run(() => _phone.OpenAppAsync(app, display, include_image, ct), ct);

    [McpServerTool(Name = "phone_open_settings", Destructive = false, OpenWorld = true)]
    [Description("Open a settings screen directly: main, battery, battery_saver, wifi, bluetooth, hotspot, mobile_network, " +
                 "data_usage, connections, airplane, nfc, display, sound, notifications, apps, app_details (needs package), " +
                 "location, security, privacy, storage, accessibility, date_time, language, developer, about. " +
                 "Returns its element list. Opening is safe; changing a setting needs the user's confirmation.")]
    public Task<CallToolResult> PhoneOpenSettings(
        [Description("Page name from the list.")] string page,
        [Description("Package name, for app_details.")] string? package = null,
        [Description(DisplayParam)] string? display = null,
        [Description(ImageParam)] bool include_image = false,
        CancellationToken ct = default)
        => Run(() => _phone.OpenSettingsAsync(page, package, display, include_image, ct), ct);

    [McpServerTool(Name = "phone_show_to_user", Destructive = false, OpenWorld = true)]
    [Description("Move the app open on the AI's hidden display to the user's screen so they can see or finish it there. " +
                 "If the app cannot be moved it is started on the user's screen instead. Afterwards tools act on the main screen.")]
    public Task<CallToolResult> PhoneShowToUser(
        [Description(ImageParam)] bool include_image = false,
        CancellationToken ct = default)
        => Run(() => _phone.ShowToUserAsync(include_image, ct), ct);

    [McpServerTool(Name = "phone_list_apps", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("List launchable apps (label and package), optionally filtered by a word in the label or package.")]
    public Task<CallToolResult> PhoneListApps(
        [Description("Optional filter.")] string? query = null,
        CancellationToken ct = default)
        => Run(() => _phone.ListAppsAsync(query, ct), ct);

    [McpServerTool(Name = "phone_status", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Answer status questions without opening screens: battery level and charging, Wi-Fi on/off and network name, " +
                 "Bluetooth, airplane mode, media and ring volume, screen on/off and locked, model and Android version, " +
                 "and the app on the user's screen and on the AI display.")]
    public Task<CallToolResult> PhoneStatus(CancellationToken ct = default)
        => Run(() => _phone.StatusAsync(ct), ct);
}
